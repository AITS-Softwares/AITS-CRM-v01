(() => {
    const form=document.getElementById("trial-signup");
    const gst=form.elements.namedItem("GSTNumber");
    const button=document.getElementById("fetch-gst");
    const status=document.getElementById("gst-fetch-status");
    let busy=false;
    button.hidden=false;
    gst.addEventListener("input",()=>{status.textContent="";status.dataset.state="";});
    button.addEventListener("click",async()=>{
        if(busy)return;
        const gstin=gst.value.trim().toUpperCase();gst.value=gstin;
        if(!/^[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z][1-9A-Z]Z[0-9A-Z]$/.test(gstin)){
            status.textContent="Enter a valid 15-character GST number.";status.dataset.state="error";gst.focus();return;
        }
        busy=true;button.disabled=true;button.textContent="Fetching…";
        status.textContent="Fetching company details…";status.dataset.state="";
        try{
            const token=form.querySelector('input[name="__RequestVerificationToken"]').value;
            const response=await fetch(form.dataset.gstLookupUrl,{method:"POST",credentials:"same-origin",headers:{"Content-Type":"application/x-www-form-urlencoded","Accept":"application/json"},body:new URLSearchParams({Gstin:gstin,__RequestVerificationToken:token})});
            if(!response.ok)throw new Error(response.status===429?"Too many requests. Please wait a minute and try again.":"Unable to fetch GST details. Please try again.");
            const result=await response.json();
            if(gst.value.trim().toUpperCase()!==gstin)return;
            if(!result.success)throw new Error(result.message);
            const details=result.data;
            for(const [field,value] of [["CompanyName",details.companyName],["CompanyAddress",details.companyAddress],["PANNumber",details.panNumber],["CompanyType",details.companyType]]){
                if(!value)continue;
                const input=form.elements.namedItem(field);
                if(input.tagName==="SELECT"&&!Array.from(input.options).some(option=>option.value===value))continue;
                input.value=value;input.dispatchEvent(new Event("input",{bubbles:true}));input.dispatchEvent(new Event("change",{bubbles:true}));
            }
            status.textContent=details.status&&details.status.toLowerCase()!=="active"?`Details fetched. GST status: ${details.status}. Please review.`:result.message;
            status.dataset.state="success";
        }catch(error){status.textContent=error.message;status.dataset.state="error";}
        finally{busy=false;button.disabled=false;button.textContent="Fetch";}
    });
})();
